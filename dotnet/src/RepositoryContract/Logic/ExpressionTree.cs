using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace System.Data.Fuse {

  /// <summary>
  /// (from 'FUSE-fx.RepositoryContract')
  /// </summary>
  public class ExpressionTree {

    /// <summary>
    /// true: AND-Relation | false: OR-Relation
    /// </summary>
    public bool MatchAll { get; set; } = true;

    /// <summary>
    /// Negates the result
    /// </summary>
    public bool Negate { get; set; } = false;

    /// <summary>
    /// Can contain ATOMIC predicates (FieldName~Value).
    /// All predicates (and subtrees) are evaluated strictly according to 'MatchAll' -
    /// this also applies to multiple predicates with the same FieldName (there is NO implicit
    /// subordinated OR for the same field; use an explicit 'SubTree' with MatchAll=false instead).
    /// NOTE: this is how all FUSE evaluators (ExpressionTreeMapper, legacy SQL compiler) have always behaved;
    /// an older version of this comment wrongly stated an implicit OR (which only the debug-output of 'ToString()' shows).
    /// A FieldName is a dot-separated navigation path; extension field names containing dots
    /// are enclosed in brackets (e.g. '[Custom.Foo]', see 'ExtensionFieldName').
    /// </summary>
    public List<FieldPredicate> Predicates { get; set; } = new List<FieldPredicate>();

    public List<ExpressionTree> SubTree { get; set; } = null;

    #region " ToString() - for DEBUGGING "

    public override string ToString() {
      // NOTE: the output format is kept 1:1 from earlier versions (backward compatibility);
      // only null-valued 'Predicates' / 'SubTree' (which caused a NullReferenceException before) are tolerated now.
      var sb = new StringBuilder(500);
      int count = 0;

      IEnumerable<FieldPredicate> predicates = this.Predicates;
      if (predicates == null) {
        predicates = new FieldPredicate[0];
      }

      foreach (string fieldName in predicates.Select((p) => p.FieldName).Distinct()) {
        var pds = predicates.Where((p) => p.FieldName == fieldName).Select((p) => p.ToString()).ToArray();
        string consolidated;
        if (pds.Length == 0) {
          consolidated = pds[0];
        }
        else {
          consolidated = "( " + string.Join(" || ", pds) + " )";
        }
        if (count > 1) {
          if (this.MatchAll) {
            sb.Append(" && ");
          }
          else {
            sb.Append(" || ");
          }
        }
        sb.Append(consolidated);
        count++;
      }

      IEnumerable<ExpressionTree> subTrees = this.SubTree;
      if (subTrees == null) {
        subTrees = new ExpressionTree[0];
      }

      foreach (ExpressionTree expre in subTrees) {
        if (count > 1) {
          if (this.MatchAll) {
            sb.Append(" && ");
          }
          else {
            sb.Append(" || ");
          }
        }
        sb.Append(expre.ToString());
        count++;
      }

      if(count > 1) {
        sb.Append( " )");
        sb.Insert(0,"( ");
      }

      return sb.ToString();
    }

    #endregion

    
    public static ExpressionTree Empty() {
      return new ExpressionTree() {
        MatchAll = true,
        Predicates = new List<FieldPredicate>()
      };
    }

    public static ExpressionTree And(params FieldPredicate[] predicates) {
      return new ExpressionTree() {
        MatchAll = true,
        Predicates = predicates.ToList()
      };
    }

    public static ExpressionTree Or(params FieldPredicate[] predicates) {
      return new ExpressionTree() {
        MatchAll = false,
        Predicates = predicates.ToList()
      };
    }

  }

}
